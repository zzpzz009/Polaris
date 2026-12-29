using C=System.Windows.Controls;
using W=System.Windows;
using M=System.Windows.Media;
using static Workspace.BoardStyle;

namespace Workspace;

internal static class SpacePreview
{
    internal static ProjectBoard Board(string root)=>new((_,_)=>{},root,preview:true,marksDirectory:root);
    internal static int Run(){
        var app=new W.Application();
        return app.Run(new W.Window{
            Title="项目中心 · 空间与归档",Width=1240,Height=840,MinWidth=520,MinHeight=480,
            WindowStartupLocation=W.WindowStartupLocation.CenterScreen,
            Content=Board(AppContext.BaseDirectory).Frame()});
    }
}

internal sealed partial class ProjectBoard
{
    readonly SpaceStore spaceStore;
    bool spaceActive,marksUnavailable;
    SpaceProject[] projects=[];
    SpaceMark[] marks=[];
    SpaceProject? spaceProject;
    string category="",state="",markFilter="";
    long spaceRevision,spaceGenerated;
    bool spaceStale;
    bool SpaceStale()=>spaceGenerated>0 && (Now-spaceGenerated>36*3600 || spaceGenerated-Now>300);
    int batchLimit;
    readonly C.StackPanel batchList=new();
    static string SizeLabel(decimal value){
        string[] units=["B","KiB","MiB","GiB","TiB","PiB","EiB","ZiB","YiB"];
        int unit=0;
        while(value>=1024 && unit<units.Length-1){value/=1024;unit++;}
        return $"{value:0.##} {units[unit]}";
    }
    void OpenSpace(){
        spaceActive=true;
        spaceRevision=spaceStore.Revision();
        spaceGenerated=0;
        spaceStale=false;
        DrawTabs();
        timing.Foreground=Muted;
        timing.Text="空间盘点";
        list.Children.Clear();body.Children.Clear();
        picker.ItemsSource=null;
        notice.Text="仅供查看和本机标记，不会修改项目文件。";
        void NoData(string heading,string text){
            Push(list,Text("  盘点项目",13,Muted,true));
            var card=Section(body,heading);
            Push(card,Text(text,14,Muted,false,true),0);
        }
        SpaceSnapshot? data;
        try{data=spaceStore.Load();}
        catch(Exception e) when(SpaceStore.ReadError(e)){
            NoData("无法读取空间盘点","请检查 space.json 是否完整、格式是否正确，然后刷新。");return;
        }
        if(data==null){NoData("尚无空间盘点数据","未找到 space.json。盘点快照就绪后，点右上角的“刷新”。");return;}
        spaceGenerated=data.Generated;
        spaceStale=SpaceStale();
        timing.Text="盘点时间  ·  "+When(data.Generated);
        if(data.Projects.Length==0){NoData("本次盘点没有项目","请核对覆盖范围，等待下一份盘点快照。");return;}
        try{marks=spaceStore.Marks();marksUnavailable=false;}
        catch(Exception e) when(SpaceStore.ReadError(e)){marks=[];marksUnavailable=true;}
        projects=data.Projects.OrderByDescending(p=>p.Bytes).ToArray();
        SelectSpace(projects.FirstOrDefault(p=>p.Id==(spaceProject?.Id??selected))??projects[0]);
    }
    void SelectSpace(SpaceProject project){
        if(spaceProject?.Id!=project.Id){category="";state="";markFilter="";}
        spaceProject=project;
        list.Children.Clear();body.Children.Clear();
        picking=true;
        picker.ItemsSource=projects;picker.SelectedItem=project;
        picking=false;
        var covered=projects.Where(p=>p.Files>0).ToArray();
        var total=covered.Sum(p=>(decimal)p.Bytes);
        var title=Text($"盘点项目   {projects.Length}",13,Muted,true);
        title.Margin=new(10,8,0,14);list.Children.Add(title);
        foreach(var p in projects){
            bool active=p==project;
            var col=new C.StackPanel();
            Push(col,Text(p.Name,14,active?Blue:Ink,true,true),5);
            var stat=Grid(-1,0);
            Add(stat,Text(p.Host,12,Muted),0);
            Add(stat,Text(p.Files==0?"未覆盖":SizeLabel(p.Bytes),13,active?Blue:Ink,true),1);
            Push(col,stat,9);
            double share=total==0 || p.Files==0?0:(double)(p.Bytes/total);
            var bar=new C.Grid{Height=4,Background=Line};
            bar.ColumnDefinitions.Add(new(){Width=new(share,W.GridUnitType.Star)});
            bar.ColumnDefinitions.Add(new(){Width=new(1-share,W.GridUnitType.Star)});
            Add(bar,new C.Border{Background=active?Blue:Paint("90AEDA"),CornerRadius=new(2)},0);
            col.Children.Add(bar);
            var jump=Button(col,()=>SelectSpace(p),active?Tint:White);
            jump.Padding=new(12);jump.BorderBrush=active?Paint("A7C6FC"):Line;
            jump.ToolTip=p.Files==0?"未覆盖，占用未知":$"占已覆盖项目逻辑大小的 {share:P1}";
            W.Automation.AutomationProperties.SetName(jump,p.Name);
            Push(list,jump,8);
        }
        var summary=new C.StackPanel();
        var pale=Paint("C3D5F2");
        string scope=$"已覆盖 {covered.Length} / {projects.Length} 个项目";
        if(covered.Length>0)scope+=$"   /   {covered.Sum(p=>(decimal)p.Files):N0} 个文件";
        Push(summary,Text(scope,13,pale,true,true),8);
        var metrics=Grid(-1,-1,-1);
        void Metric(int i,string name,string value,M.Brush color){
            var cell=new C.StackPanel();
            Push(cell,Text(value,21,color,true,true),2);
            cell.Children.Add(Text(name,12,pale,false,true));
            Add(metrics,cell,i);
        }
        Metric(0,"文件逻辑占用",covered.Length==0?"占用未知":SizeLabel(total),White);
        Metric(1,"已核实重复",covered.Any(p=>p.DuplicatesChecked)?SizeLabel(covered.Where(p=>p.DuplicatesChecked).Sum(p=>(decimal)p.Duplicates)):"待核",Paint("87E4D6"));
        Metric(2,"预计可释放","待核",Paint("FFDA96"));
        Push(summary,metrics,12);
        Push(summary,new C.Border{Background=Paint("3B5272"),Height=1},9);
        Push(summary,Text("源盘实际释放  0 B     /     全局净节省  0 B     ·     重复文件仍可能需要保留。",12,pale,false,true),0);
        Push(body,new C.Border{Background=Paint("203858"),Child=summary,CornerRadius=new(11),Padding=new(19,14,19,14)});

        if(spaceStale)Push(body,Text("盘点时间过期或异常，数据仅供对照，不能作为处置依据。仍可添加本机标记，请核对定时任务。",13,Red,true,true));
        var info=new C.StackPanel();
        Push(info,Text(project.Name,17,Ink,true,true),5);
        string amount=project.Files==0?"未知":SizeLabel(project.Bytes);
        string count=project.Files==0?"未覆盖":$"{project.Files:N0} 个文件";
        string duplicates=project.DuplicatesChecked && project.Files>0?SizeLabel(project.Duplicates):"待核";
        Push(info,Text($"{project.Host}  ·  {project.State}    /    {count}    /    占用 {amount}    /    已核实重复 {duplicates}",13,Blue,true,true),7);
        Push(info,Text("覆盖范围　"+project.Coverage,13,Muted,false,true),0);
        Push(body,Box(info,pad:15));
        notice.Text="批次可能重叠，涉及大小不能相加。标记仅保存在本机，不会改动项目文件。";
        body.Children.Add(batchList);
        ShowBatches(project);
        detail.ScrollToTop();
    }
    void ShowBatches(SpaceProject project,bool more=false){
        if(!more)batchLimit=20;
        batchList.Children.Clear();
        var noted=marks.Where(m=>m.Project==project.Id).ToDictionary(m=>(m.Batch,m.Stamp),m=>m.Choice);
        string Label(SpaceBatch b)=>noted.GetValueOrDefault((b.Id,b.Stamp)) switch{
            "待核"=>"待我核对","保留"=>"已保留","排除"=>"已排除",_=>"未标记"};
        var filtered=project.Batches.Where(b=>(category==""||category==b.Category) && (state==""||state==b.Status)
            && (markFilter==""||Label(b)==markFilter)).OrderBy(b=>Label(b) switch{
                "待我核对"=>0,"未标记"=>1,_=>2}).ToArray();
        var controls=new C.StackPanel();
        void Filter(string label,string[] options,string active,Action<string> choose){
            var row=Grid(50,-1);
            Add(row,Text(label,13,Muted,true),0);
            var panel=new C.WrapPanel();
            foreach(string item in options.Prepend("")){
                bool on=active==item;
                var b=Button(Text(item==""?"全部":item,13,on?White:Ink,on),()=>{
                    choose(item);ShowBatches(project);
                },on?Blue:White);
                b.Padding=new(10,4,10,4);
                b.Margin=new(0,2,4,2);
                panel.Children.Add(b);
            }
            Add(row,panel,1);controls.Children.Add(row);
        }
        Filter("类别",SpaceStore.Categories,category,x=>category=x);
        Filter("状态",SpaceStore.States,state,x=>state=x);
        Filter("标记",["待我核对","未标记","已保留","已排除"],markFilter,x=>markFilter=x);
        Push(batchList,Box(controls,pad:10));
        Push(batchList,Text($"匹配 {filtered.Length} / {project.Batches.Length} 批    ·    待我核对优先，批次可能重叠，涉及大小不能相加。",12,Muted,false,true));
        if(marksUnavailable)Push(batchList,Text("本机标记无法读取，已暂停标记。请检查文件后刷新。",13,Red,true,true));
        if(filtered.Length==0){
            Push(batchList,Text(project.Batches.Length==0?"本项目暂无批次。":"没有符合条件的批次，试试选择“全部”。",14,Muted));
            return;
        }
        foreach(var batch in filtered.Take(batchLimit))BatchCard(project,batch);
        if(filtered.Length>batchLimit)Push(batchList,Button(Text("再看 20 个批次",13,Blue),()=>{
            batchLimit+=20;ShowBatches(project,true);
        }));
    }
    void BatchCard(SpaceProject project,SpaceBatch batch){
        var card=new C.StackPanel();
        var header=Grid(0,12,-1);
        var (fg,bg)=batch.Status switch{
            "待核"=>(Amber,Warm),"保护"=>(Green,Paint("E5F6F0")),_=>(Blue,Tint)};
        Add(header,Pill(batch.Status,fg,bg),0);
        Add(header,Text(batch.Title,15,Ink,true,true),2);
        Push(card,header,5);
        Push(card,Text($"{batch.Category}   ·   {batch.Count:N0} 项   ·   涉及 {SizeLabel(batch.Bytes)}",13,Muted,false,true),12);
        void Fact(string name,string value){
            var line=Grid(80,-1);
            var label=Text(name,13,Muted);label.VerticalAlignment=W.VerticalAlignment.Top;
            Add(line,label,0);Add(line,Text(string.IsNullOrWhiteSpace(value)?"未提供":value,13,Ink,false,true),1);
            Push(card,line,6);
        }
        Fact("判断依据",batch.Reason);
        Fact("需保留",batch.Keep);
        Fact("待补证据",batch.Missing);
        Fact("追溯说明",batch.Trace);
        Fact("文件抽样",batch.Samples.Length==0?"暂无抽样":string.Join("\n",batch.Samples));
        Push(card,new C.Border{Background=Line,Height=1,Margin=new(0,6,0,8)});
        var actions=new C.WrapPanel();
        var hint=Text("",12,Muted,false,true);
        void Mark(string? choice,SpaceMark? seen){
            try{
                spaceStore.Save(project.Id,batch,choice,seen);
                marks=spaceStore.Marks();
                if(markFilter!="")ShowBatches(project,true);
                else DrawMarks();
            }catch(InvalidOperationException){
                hint.Text="批次或本机标记已变化，请刷新后重新核对。";hint.Foreground=Amber;
                actions.IsEnabled=false;
            }catch(Exception e) when(SpaceStore.ReadError(e)){
                hint.Text="无法保存本机标记，请检查文件后刷新。";hint.Foreground=Red;
            }
        }
        void DrawMarks(){
            actions.Children.Clear();
            var old=marks.FirstOrDefault(m=>m.Project==project.Id && m.Batch==batch.Id);
            var choice=old?.Stamp==batch.Stamp?old.Choice:null;
            foreach(string label in new[]{"待核","保留","排除","撤销"}){
                bool on=choice==label;
                var b=Button(Text(label=="待核"?"标为待核":label,13,on?White:Blue,true),()=>Mark(label=="撤销"?null:label,old),on?Blue:Tint);
                b.IsEnabled=!marksUnavailable && (label!="撤销" || old!=null);
                b.Margin=new(0,0,6,0);
                actions.Children.Add(b);
            }
            hint.Foreground=Muted;
            hint.Text=marksUnavailable?"本机标记不可用":choice!=null?$"本机已标记为“{choice}”，不会执行文件操作。":
                old!=null?"批次内容已变化，原标记已失效。":"只记录本机判断，不会移动或删除文件。";
        }
        DrawMarks();
        Push(card,actions,6);Push(card,hint,0);
        Push(batchList,Box(card,pad:16));
    }
}
