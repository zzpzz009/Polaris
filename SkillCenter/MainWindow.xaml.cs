using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace SkillCenter;

internal sealed record DirectoryRow(string Label,int Count,string Tip,Root? Root);
internal sealed record Listing(Skill Item,List<Skill> Family,string State)
{
    public string Title=>string.IsNullOrEmpty(Item.Name)?Item.Folder:Item.Name;
    public string Agent=>Item.Root.Agent;
    public bool Shared=>Family.Count(x=>x.Physical==Item.Physical)>1;
    public string Label=>$"{Agent}   ·   {(Item.Version.Length==0?"未标版本":Item.Version)}   ·   {Item.Path}";
    public string Color=>State switch{
        "同文异包" or "正文有别" or "读取不全"=>"#9A5414",
        "内容一致" or "共享实体"=>"#00786E",_=>"#617485"};
}

internal sealed record ImpactRow(Skill Item,SyncAdvice Advice,bool Current)
{
    public string Heading=>Item.Root.Agent+(Item.Version.Length==0?"":"  ·  "+Item.Version)+(Current?"  ·  当前":"");
    public Visibility CompareVisibility=>Current?Visibility.Collapsed:Visibility.Visible;
    public string Tint=>Advice.Attention?"#FFF0D7":"#E7F1F6";
    public string Ink=>Advice.Attention?"#88480F":"#315D77";
}

public partial class MainWindow:Window
{
    readonly List<Root> roots;
    readonly Ledger ledger;
    readonly SkillDisplay display;
    readonly Func<CancellationToken,Task<SyncSnapshot>>? readSync;
    SyncSnapshot? sync;
    int syncRevision;
    bool readingSync;
    readonly CancellationTokenSource closed=new();
    Inventory inventory=new([],[]);
    List<Listing> all=[];
    Listing? Selected=>Results.SelectedItem as Listing;
    bool updating,probing,saving;
    int revision;
    CancellationTokenSource? comparison;
    string? baseline,proposed;
    Skill? candidateSnapshot,baseSnapshot;
    string? changedCandidate,changedBase;
    sealed class InputChanged(Skill input,Skill? other=null)
        :IOException((other==null?input.Root.Agent:"候选与基准")+"文件已变化，请重新扫描并重新选择。")
    {
        public Skill Input {get;}=input;
        public Skill? Other {get;}=other;
    }
    DateTime scanned;
    internal Task Ready {get;private set;}=Task.CompletedTask;
    internal MainWindow(List<Root> roots,string data,Func<CancellationToken,Task<SyncSnapshot>>? readSync=null)
    {
        InitializeComponent();
        this.roots=roots;
        display=new SkillDisplay(data);
        this.readSync=readSync;
        ledger=new(data);
        ledger.Load();
        Configure(PairTable,false);
        Configure(PreviewTable,true);
        Loaded+=(_,_)=>Ready=Reload();
        Closing+=(_,e)=>{
            if(saving){e.Cancel=true;return;}
            if(!probing)return;
            e.Cancel=true;
            closed.Cancel();
        };
        Closed+=(_,_)=>closed.Cancel();
    }

    static void Configure(DataGrid grid,bool preview)
    {
        void Column(string name,string property,int size) =>
            grid.Columns.Add(new DataGridTextColumn{Header=name,Binding=new Binding(property),
                Width=size==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(size),MinWidth=size==0?152:size});
        Column("文件路径","File",0);
        Column(preview?"预演":"差异","Action",89);
        Column("当前","Current",103);
        Column(preview?"候选":"对照","Next",103);
        Column("说明","Note",preview?230:112);
    }

    async void Refresh_Click(object sender,RoutedEventArgs args)=>await Reload();
    internal async Task Reload()
    {
        var path=Selected?.Item.Path;
        var agent=(Agents.SelectedItem as DirectoryRow)?.Root;
        updating=true;
        Detail.Visibility=Visibility.Collapsed;
        ClearPreview();
        Empty.Text="正在读取文件并计算摘要…";
        Status.Text="正在只读盘点";
        Refresh.IsEnabled=AddRoot.IsEnabled=Agents.IsEnabled=Results.IsEnabled=false;
        sync=null;
        int request=++syncRevision;
        readingSync=true;
        var reading=ReadSnapshot();
        try{
            inventory=await Task.Run(()=>InventoryScanner.Scan(roots,closed.Token));
            all=inventory.Items.OrderBy(x=>x.Name,Review.Names).ThenBy(x=>x.Root.Agent).Select(s=>{
                var family=inventory.Items.Where(x=>Review.Related(s,x)).ToList();
                var state=inventory.Incomplete && family.Count==1?"读取不全":Review.Classify(s,family);
                return new Listing(s,family,state);
            }).ToList();
            var dirs=new List<DirectoryRow>{new("全部入口",all.Count,"显示全部已发现入口",null)};
            foreach(var root in roots)
                dirs.Add(new(root.Agent,all.Count(x=>root.Directory==x.Item.Root.Directory),root.Directory,root));
            Agents.ItemsSource=dirs;
            Agents.SelectedItem=dirs.FirstOrDefault(x=>x.Root==agent)??dirs[0];
            scanned=DateTime.Now;
            Counts.Text=$"{all.Count} 个入口\n{all.Select(x=>x.Item.Physical).Distinct(StringComparer.Ordinal).Count()} 个实际目录\n{all.Select(x=>x.Item.Folder).Distinct(Review.Names).Count()} 个目录名";
            var count=inventory.Warnings.Count;
            Report.Content=count==0?"扫描记录":$"扫描记录 · {count} 条提示";
            Status.Text=(inventory.Incomplete?"清点不完整，请查看扫描记录。  ":"")+$"{scanned:HH:mm:ss}   已扫描 {roots.Count} 处目录    ·    文件状态以扫描时为准    ·    未修改任何技能";
        }catch(OperationCanceledException){return;}
        catch(Exception ex){
            all=[];
            Agents.ItemsSource=null;
            Counts.Text="扫描未完成";
            Status.Text="扫描失败 · "+ex.Message;
            inventory=new([], [ex.Message]);
        }finally{
            updating=false;
            Refresh.IsEnabled=AddRoot.IsEnabled=Agents.IsEnabled=Results.IsEnabled=true;
        }
        ApplyFilter(path);
        var result=await reading;
        if(request!=syncRevision || closed.IsCancellationRequested)return;
        readingSync=false;
        sync=result;
        if(Selected is {} row)ShowImpact(row);
    }

    async Task<SyncSnapshot?> ReadSnapshot()
    {
        if(readSync==null)return null;
        try{return await readSync(closed.Token);}
        catch(Exception){return null;} // An unavailable or incompatible service must not block local comparison.
    }

    internal void InvalidateSync()
    {
        syncRevision++;
        readingSync=false;
        sync=null;
        if(!updating && Selected is {} row)ShowImpact(row);
    }

    void AgentChanged(object sender,SelectionChangedEventArgs args)=>ApplyFilter();
    void SearchChanged(object sender,RoutedEventArgs args)=>ApplyFilter();
    void ApplyFilter(string? path=null)
    {
        if(!IsLoaded || updating)return;
        var root=(Agents.SelectedItem as DirectoryRow)?.Root;
        var query=Search.Text.Trim();
        Hint.Visibility=query.Length==0?Visibility.Visible:Visibility.Collapsed;
        var rows=all.Where(r=>{
            var s=r.Item;
            if(root!=null && s.Root.Directory!=root.Directory)return false;
            if(query.Length>0 && !string.Join(" ",s.Name,s.Description,display.Describe(s.Name,s.Description).Summary,s.Folder,s.Root.Agent,s.Path,s.Source,s.Root.Owner,r.State)
                .Contains(query,StringComparison.OrdinalIgnoreCase))return false;
            return Filter.SelectedIndex switch{
                1=>r.Family.Count>1,2=>r.State=="同文异包",3=>r.State=="正文有别",4=>r.Shared,
                5=>r.State=="读取不全",6=>s.Files.Any(f=>Review.Tag(f.Relative)=="脚本"),
                7=>s.Files.Any(f=>Review.Tag(f.Relative)=="备份"),8=>s.Root.Owner!="未认领",_=>true};
        }).ToList();
        Results.ItemsSource=rows;
        Results.SelectedItem=rows.FirstOrDefault(x=>path==x.Item.Path)??rows.FirstOrDefault();
        if(Selected!=null)Results.ScrollIntoView(Selected);
        else{Empty.Text=all.Count==0?"未读到技能，请查看扫描记录。":"没有匹配项，请调整筛选条件。";Detail.Visibility=Visibility.Collapsed;}
    }

    void SelectionChanged(object sender,SelectionChangedEventArgs args)
    {
        ClearPreview();
        var row=Selected;
        if(row==null || updating)return;
        var s=row.Item;
        Empty.Text="";
        Detail.Visibility=Visibility.Visible;
        Identity.Text=$"{row.Agent}    /    {row.State}    /    {(s.Version.Length==0?"未标版本":s.Version)}    /    {s.Files.Count} 个文件";
        TitleText.Text=row.Title;
        TitleText.ToolTip=row.Title;
        Intro.Text=display.Describe(s.Name,s.Description).Summary;
        ShowImpact(row);
        Location.Text=$"{s.Root.Owner}    ·    {(s.Source.Length==0?"来源未确认":"来源线索 "+s.Source)}\n入口  {s.Path}"+
            (s.Linked || s.Physical!=s.Path?$"\n指向  {s.Physical}":"")+
            (s.Issues.Count>0?"\n"+string.Join("\n",s.Issues):"");
        Files.ItemsSource=s.Files.Select(f=>new {File=f.Relative,Type=Review.Tag(f.Relative),Size=f.Bytes,Hash=f.Hash[..10]})
            .Concat(s.Directories.Select(d=>new {File=d+"/",Type="目录",Size=0L,Hash="—"}))
            .OrderBy(f=>f.File,StringComparer.Ordinal);
        var others=all.Where(x=>x!=row && row.Family.Contains(x.Item))
            .OrderBy(x=>x.Item.Physical==s.Physical).ToList();
        Peers.ItemsSource=others;
        Peers.SelectedIndex=others.Count>0?0:-1;
        Peers.IsEnabled=others.Count>0;
        ShowPair();
        Client.Text=Proof.Text="";
        Level.SelectedIndex=0;
        DisplayEvidence();
    }
    void ShowImpact(Listing row)
    {
        var family=row.Family;
        int folders=family.Select(s=>s.Physical).Distinct(StringComparer.Ordinal).Count();
        string scope=$"{family.Count} 个关联入口，{folders} 个实际目录";
        SyncSummary.Text=sync==null?scope+(readingSync?"   ·   正在核对同步状态":"   ·   同步状态未核实"):
            $"{scope}   ·   Skillshare 已配置 {sync.TargetCount} 个目标，来源库 {sync.SourceCount} 项";
        var hints=new List<string>();
        if(sync==null && !readingSync)hints.Add("请检查官方服务并重新扫描。仍可查看本机文件差异。");
        var pending=sync?.Pending(row.Item)??[];
        PendingTargets.Visibility=pending.Length>0?Visibility.Visible:Visibility.Collapsed;
        PendingTargets.Text=pending.Length==0?"":$"官方预览还列出同名目录 {row.Item.Folder} ，可能新增或恢复到 {string.Join("、",pending)}。请核对是否同源。";
        if(inventory.Incomplete || row.State=="读取不全")hints.Add("盘点不完整，请先查看扫描记录。");
        else if(family.Count>1)hints.Add(row.State switch{
            "共享实体"=>"这些入口共用同一目录，改一处会影响其他入口。",
            "内容一致"=>"当前文件相同，但各份副本可能独立变化。请先确定由谁维护。",
            "同文异包"=>"技能说明相同，附带文件不同。请对比脚本和资源，保留各端需要的文件。",
            _=>"技能正文存在差异。先对比内容并确认来源，再决定是否统一。"});
        if(family.Any(s=>s.Root.Owner!="未认领" || s.Source.Length>0 ||
            s.Files.Any(f=>f.Relative==".ego-managed-skill")))
            hints.Add("发现外部维护线索，先核实原安装渠道，避免重复更新。");
        if(folders<family.Count && folders>1)hints.Add("部分入口共用同一目录，改动会相互影响。");
        if(sync?.SourceCount==0)hints.Add("来源库为空。如需管理本地副本，请先在官方「目标」页核对收集范围。");
        if(hints.Count==0)hints.Add("按当前入口和官方同步预览核对。目录存在不代表客户端已加载。");
        SyncGuidance.Text=string.Join(" ",hints);
        ImpactRows.ItemsSource=family.OrderByDescending(s=>s==row.Item).Select(s=>
            new ImpactRow(s,s.Issues.Count>0
                ?new("需核实","这个入口读取不完整，请先检查文件。",true)
                :sync?.Explain(s)??(readingSync?new("正在核对","正在读取官方同步预览。",false):
                new("未核实","暂时无法判断普通同步的结果。",true)),s==row.Item)).ToList();
        ImpactScroll.ScrollToTop();
    }

    void CompareEntry_Click(object sender,RoutedEventArgs args)
    {
        if(sender is not Button {DataContext:ImpactRow target})return;
        var peer=Peers.Items.Cast<Listing>().FirstOrDefault(p=>p.Item==target.Item);
        if(peer==null)return;
        Peers.SelectedItem=peer;
        CompareTab.IsSelected=true;
    }

    void PairChanged(object sender,SelectionChangedEventArgs e)=>ShowPair();
    void ShowPair()
    {
        PairTable.ItemsSource=null;
        if(Selected is not {} a || Peers.SelectedItem is not Listing b){
            PairInfo.Text=inventory.Incomplete?"清点不完整，无法确认是否有其他入口。":"未发现同名或共用入口。可以在升级预演中选择本机候选包。";
            return;
        }
        var plan=Review.Compare(a.Item,b.Item,null,a.Family,false);
        PairInfo.Text=(a.Item.Physical==b.Item.Physical?"同一实际目录，保留两个访问入口":"不同实体，仅比较内容，不推断同源")+
            "    ·    "+plan.Summary+"\n"+b.Item.Path+"\n"+string.Join(" ",plan.Alerts);
        PairTable.ItemsSource=plan.Changes;
    }
    void DisplayEvidence()
    {
        if(Selected is not {} row)return;
        var sections=row.Family.Select(s=>{
            var items=ledger.Items.Where(o=>o.Path==s.Path).Reverse()
                .Select(o=>o.Describe(s)).ToList();
            var digest=s.Issues.Count>0?"读取不全":Review.Fingerprint(s)[..12];
            var version=s.Version.Length==0?"未标版本":s.Version;
            return $"{s.Root.Agent}    ·    {version}    ·    整包 {digest}    ·    {s.Root.Owner}\n{s.Path}\n"+(items.Count>0?"人工记录    "+string.Join("\n",items):"已发现文件，加载和调用未验证");
        });
        Evidence.Text=$"{row.Family.Count} 个入口    ·    {row.Family.Select(s=>s.Physical).Distinct(StringComparer.Ordinal).Count()} 个实际目录。版本号相同也需核对端侧文件。\n\n"+
            string.Join("\n\n",sections)+"\n\nToday · 未核实技能入口。CLI 证据不代表桌面版。"+
            (ledger.Error==null?"":"\n记录读取失败 · "+ledger.Error);
    }
    async void Record_Click(object sender,RoutedEventArgs args)
    {
        if(saving || Selected is not {} row)return;
        saving=true;
        var client=Client.Text;
        var level=Level.SelectedIndex;
        var proof=Proof.Text;
        Record.IsEnabled=false;
        try{
            var s=await Task.Run(()=>InventoryScanner.Read(row.Item.Root,row.Item.Path,closed.Token));
            if(!Review.Same(row.Item,s))throw new IOException("目录已变化，请重新扫描后再核实。");
            ledger.Save(s,client,level,proof);
            if(Selected==row && Client.Text==client && Level.SelectedIndex==level && Proof.Text==proof)Proof.Clear();
            DisplayEvidence();
            Status.Text=$"已保存 {row.Agent} · {row.Title} 的人工记录。客户端升级后请再次核对。";
        }catch(Exception e){if(!closed.IsCancellationRequested)ShowReport("记录未保存",e.Message);}
        finally{saving=false;Record.IsEnabled=true;}
    }
    string? Choose(string title)
    {
        var dialog=new OpenFolderDialog{Title=title};
        return dialog.ShowDialog(this)==true?dialog.FolderName:null;
    }
    async void Add_Click(object sender,RoutedEventArgs args)
    {
        if(Choose("选择本机技能目录或插件目录（仅本次会话）") is not {} path)return;
        if(roots.Any(x=>x.Directory==path) || all.Any(x=>x.Item.Path==path)){
            Status.Text="目录已在清单中。";
            return;
        }
        roots.Add(new("其他 · "+Path.GetFileName(path),path,"外部维护"));
        await Reload();
    }
    void Report_Click(object sender,RoutedEventArgs args)
    {
        ShowReport("扫描记录",$"最近盘点  {scanned:yyyy-MM-dd HH:mm:ss}\n\n"+
            string.Join("\n",roots.Select(r=>$"{r.Agent} · {all.Count(x=>r.Directory==x.Item.Root.Directory)} 个入口\n{r.Directory}\n"))+
            "\n扫描提示\n"+(inventory.Warnings.Count==0?"无":string.Join("\n",inventory.Warnings))+
            "\n\n目录名仅用于归类，不代表客户端实际加载。Today 尚未确认本机入口。");
    }
    async void Probe_Click(object sender,RoutedEventArgs args)
    {
        var dialog=new OpenFileDialog{Title="选择可信的官方 skillshare.exe 进行隔离检查",Filter="Skillshare|skillshare.exe"};
        if(dialog.ShowDialog(this)!=true)return;
        await ConfirmProbe(dialog.FileName);
    }

    internal async Task ConfirmProbe(string path)
    {
        if(MessageBox.Show(this,$"即将运行所选程序。请确认来自可信的官方安装渠道。\n{path}\n\n只检查版本、隔离样例状态与同步预演。","检查 Skillshare",
            MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        await ProbeConfirmed(path);
    }

    internal async Task ProbeConfirmed(string path)
    {
        if(probing || closed.IsCancellationRequested)return;
        probing=true;
        Probe.IsEnabled=false;
        Probe.Content="正在检查…";
        try{
            var report=await SkillshareProbe.CheckAsync(path,closed.Token);
            if(!closed.IsCancellationRequested)ShowReport("Skillshare 兼容性",report+
                "\n\n程序升级请使用原安装渠道。独立发行版仅升级程序可用 skillshare upgrade --cli。\n升级后请重新检查。中心不会替你升级或发布。");
        }catch(Exception ex){if(!closed.IsCancellationRequested)ShowReport("未完成检查",ex.Message);}
        finally{
            probing=false;
            Probe.IsEnabled=true;
            Probe.Content="Skillshare 检查";
            if(closed.IsCancellationRequested)await Dispatcher.InvokeAsync(Close);
        }
    }

    void ShowReport(string title,string text)
    {
        var box=new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(18),
            VerticalContentAlignment=VerticalAlignment.Top,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        new Window{Owner=this,Title=title,Content=box,FontFamily=FontFamily,FontSize=14,
            Width=650,Height=450,WindowStartupLocation=WindowStartupLocation.CenterOwner}.ShowDialog();
    }

    void TabChanged(object sender,SelectionChangedEventArgs args)
    {
        if(args.Source==Views && PreviewTab.IsSelected && proposed!=null)
            InvalidatePlan("返回预演页后，请重新核对当前目录。");
    }
    void ClearPreview()
    {
        baseline=proposed=null;
        candidateSnapshot=baseSnapshot=null;
        changedCandidate=changedBase=null;
        InvalidatePlan("选择含 SKILL.md 的本地候选文件夹。可另选上次分发的基准包来识别手改。本页只比较文件，不执行更新。");
    }
    void InvalidatePlan(string text)
    {
        comparison?.Cancel();
        revision++;
        PreviewTable.ItemsSource=null;
        PreviewInfo.Text=text;
        Recheck.IsEnabled=proposed!=null;
    }
    void Reset_Click(object sender,RoutedEventArgs e)=>ClearPreview();
    async void Propose_Click(object sender,RoutedEventArgs e)
    {
        if(Choose("选择候选技能文件夹") is not {} path)return;
        candidateSnapshot=null;
        changedCandidate=null;
        await CompareAsync(path,baseline);
    }
    async void Base_Click(object sender,RoutedEventArgs e)
    {
        if(Choose("选择上次已分发版本的技能文件夹") is not {} path)return;
        baseSnapshot=null;
        changedBase=null;
        if(proposed!=null)await CompareAsync(proposed,path);
        else{baseline=path;InvalidatePlan("已选基准 · "+path+"\n请继续选择候选包。");}
    }
    async void Recheck_Click(object sender,RoutedEventArgs e)
    {
        if(proposed!=null)await CompareAsync(proposed,baseline);
    }

    internal async Task CompareAsync(string folder,string? known)
    {
        if(Selected is not {} row)return;
        proposed=folder;baseline=known;
        InvalidatePlan("正在重新读取当前文件和候选版本…");
        var rev=revision;
        using var request=CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
        comparison=request;
        // Remember each readable input even if its counterpart is unavailable.
        async Task<Skill> Observe(string label,string path,Skill? previous,bool isBase)
        {
            var skill=await Task.Run(()=>InventoryScanner.Read(new(label,path),path,request.Token));
            request.Token.ThrowIfCancellationRequested();
            if(skill.Issues.Count>0)throw new IOException(label+"读取不完整。");
            if((isBase?changedBase:changedCandidate)==skill.Path ||
               (previous!=null && previous.Path==skill.Path && !Review.Same(previous,skill))){
                if(isBase)changedBase=skill.Path;
                else changedCandidate=skill.Path;
                throw new InputChanged(skill);
            }
            if(rev==revision){
                if(isBase)baseSnapshot=skill;
                else candidateSnapshot=skill;
            }
            return skill;
        }
        try{
            var snapshot=roots.ToList();
            var proposal=Observe("候选",folder,candidateSnapshot,false);
            var prior=known==null?null:Observe("基准",known,baseSnapshot,true);
            if(prior!=null)await Task.WhenAll(proposal,prior);
            var candidate=await proposal;
            var original=prior==null?null:await prior;
            request.Token.ThrowIfCancellationRequested();
            var result=await Task.Run(()=>{
                var fresh=InventoryScanner.Scan(snapshot,request.Token);
                // Mark changed inputs before a broader scan error can hide their identity.
                bool candidateConflict=fresh.Conflicts(candidate);
                bool baseConflict=original!=null && fresh.Conflicts(original);
                if(candidateConflict)throw new InputChanged(candidate,baseConflict?original:null);
                if(baseConflict)throw new InputChanged(original!);
                var peers=fresh.Items.Where(x=>Review.Related(x,row.Item)).ToList();
                var current=peers.Find(x=>x.Path==row.Item.Path);
                // A missing name can conceal a peer. Check all entrances against the scan.
                var before=inventory.Items.ToDictionary(x=>x.Path,StringComparer.Ordinal);
                if(inventory.Incomplete || fresh.Incomplete || current==null || peers.Count!=row.Family.Count ||
                    before.Count!=fresh.Items.Count || fresh.Items.Any(x=>!before.TryGetValue(x.Path,out var priorItem) || !Review.Same(x,priorItem)) ||
                    !fresh.Warnings.Order().SequenceEqual(inventory.Warnings.Order()))
                    throw new IOException("当前或相关入口已变化或读取不完整，请重新扫描。");
                // Reopen external inputs too, including a candidate outside the scanned roots.
                void VerifyInput(Skill input)
                {
                    try{
                        var again=InventoryScanner.Read(input.Root,input.Path,request.Token);
                        if(Review.Same(input,again))return;
                    }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
                        throw new IOException(input.Root.Agent+"读取不完整，请重新选择。",e);
                    }
                    throw new InputChanged(input);
                }
                VerifyInput(candidate);
                if(original!=null)VerifyInput(original);
                if(original!=null && (original.Physical==current.Physical ||
                    original.Physical==candidate.Physical))
                    throw new IOException("基准须为独立保存的旧版本。");
                if(original!=null && Review.OverlapConflict(original,candidate))
                    throw new IOException("基准与候选的重叠文件不一致，请重新选择。");
                return Review.Compare(current,candidate,original,peers,true);
            });
            if(rev!=revision || Selected!=row)return;
            PreviewTable.ItemsSource=result.Changes;
            PreviewInfo.Text=$"{DateTime.Now:HH:mm:ss}  只读快照   ·   {result.Summary}\n"+
                string.Join("\n",result.Alerts)+
                $"\n涉及入口  {string.Join("、",row.Family.Where(s=>row.Item.Physical==s.Physical).Select(s=>s.Root.Agent))}"+
                $"\n候选  {(candidate.Version.Length>0?candidate.Version:"未标版本")}  ·  {folder}\n基准  {known??"未选择"}";
            PreviewInfo.ScrollToHome();
        }catch(Exception ex){
            if(rev==revision){
                if(ex is InputChanged change){
                    foreach(var input in new[]{change.Input,change.Other}){
                        if(input==null)continue;
                        if(input.Root.Agent=="候选")changedCandidate=input.Path;
                        else changedBase=input.Path;
                    }
                }
                InvalidatePlan("无法预演 · "+ex.Message);
            }
        }finally{
            if(comparison==request)comparison=null;
        }
    }
}
