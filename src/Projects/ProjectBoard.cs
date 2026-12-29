using C=System.Windows.Controls;
using W=System.Windows;
using M=System.Windows.Media;
using static Workspace.BoardStyle;

namespace Workspace;

internal sealed partial class ProjectBoard:C.Grid
{
    static readonly M.Brush Paper=Paint("F5F7FB"),Soft=Paint("F7F9FD"),Warm=Paint("FFF5E4");
    static readonly string[] Tabs=["项目概览","最近变化","待确认","独立复盘","项目记录"];
    readonly C.StackPanel list=new(),body=new();
    readonly C.TextBlock timing=Text("",12,Muted),notice=Text("",12,Muted);
    readonly C.ComboBox picker=new(){MinWidth=130,MaxWidth=220,VerticalAlignment=W.VerticalAlignment.Center,Visibility=W.Visibility.Collapsed};
    readonly C.Grid split=Grid(252,14,-1),toolbar=Grid(-1,-1,-1.25,-1,-1,-1.35);
    readonly C.ScrollViewer detail;
    readonly Action<int,string> badge;
    readonly ProjectStore store;
    readonly Action<ProjectSnapshot,ProjectFeedback> persist;
    readonly Func<ProjectSnapshot?> read;
    internal bool Busy=>reading||saving;
    ProjectSnapshot? snapshot;
    string selected="",stamp="",message="",focusedIssue="";
    int tab,shown=20;
    bool reading,saving,compact,picking;
    internal ProjectItem Current=>snapshot!.Feed.Projects.First(p=>p.Id==selected);
    static long Now=>DateTimeOffset.Now.ToUnixTimeSeconds();
    static string When(long time)=>time==0?"—":DateTimeOffset.FromUnixTimeSeconds(time).ToLocalTime().ToString("MM/dd HH:mm");
    static string Health(ProjectFeed f,ProjectItem p,long now){
        if(f.Stopped || now>=f.End)return "已停止";
        if(p.Rounds==0 || p.Cut==0)return "无采样";
        if(now-p.Cut>55*60 || p.Cut>now+60)return "数据过期";
        if(p.Errors>0 || p.Missing>0 || p.Status.Contains("不完整") ||
            new[]{"读取异常","读取失败","采样异常","校验未通过","不同步","采样资料不完整"}.Any(p.Note.Contains) ||
            p.Reviews.Any(r=>r.State.Contains("失败")||r.State.Contains("待复核")||r.State.Contains("超时")||
                r.State is "未覆盖" or "未找到预检"||r.State.Contains("无法核对")))return "需检查";
        return "观察中";
    }
    static C.Border Pill(string label,M.Brush color,M.Brush bg)=>new(){
        Child=Text(label,12,color,true),Background=bg,Padding=new(9,4,9,4),CornerRadius=new(6),
        VerticalAlignment=W.VerticalAlignment.Center,HorizontalAlignment=W.HorizontalAlignment.Left};
    static void Push(C.Panel panel,W.FrameworkElement element,double gap=10){
        element.Margin=new(0,0,0,gap);panel.Children.Add(element);
    }
    static C.StackPanel Section(C.Panel parent,string heading){
        var box=new C.StackPanel();
        Push(parent,Box(box,pad:17),12);
        Push(box,Text(heading,15,Ink,true,true));
        return box;
    }
    internal C.Border Frame()=>new(){Child=this,Padding=new(20,7,20,14),Background=Paper,UseLayoutRounding=true};
    internal ProjectBoard(Action<int,string> update,string? home=null,Action<ProjectSnapshot,ProjectFeedback>? write=null,Func<ProjectSnapshot?>? load=null,
        bool preview=false,string? marksDirectory=null){
        // The worker and desktop may see different virtualized LocalAppData folders.
        string spaceHome=home??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".agent-autoloop","space-audit","dashboard");
        spaceStore=new(spaceHome,marksDirectory??spaceHome,preview);
        home??=Program.Home;
        badge=update;store=new(home);persist=write??store.Save;read=load??store.Load;
        Background=Paper;MaxWidth=1540;
        W.Documents.TextElement.SetFontFamily(this,new M.FontFamily("Microsoft YaHei UI"));
        foreach(var h in new W.GridLength[]{new(62),new(1,W.GridUnitType.Star),new(30)})RowDefinitions.Add(new(){Height=h});
        var head=Grid(124,-1,0);
        Add(head,Text("项目中心",23,Ink,true),0);Add(head,timing,1);Add(head,picker,1);
        var refresh=Button(Text("↻  刷新",13,Blue),async ()=>{
            if(spaceActive)OpenSpace();
            else await RefreshAsync(true);
        });
        refresh.VerticalAlignment=W.VerticalAlignment.Center;
        Add(head,refresh,2);Add(this,head,0);Add(this,split,0,1);Add(this,notice,0,2);
        Add(split,Box(Scroll(list),pad:9),0);
        var right=new C.Grid();
        right.RowDefinitions.Add(new(){Height=new(48)});
        right.RowDefinitions.Add(new());
        Add(right,Box(toolbar,pad:4),0);
        detail=Scroll(body);detail.Margin=new(0,10,0,0);
        Add(right,detail,0,1);Add(split,right,2);
        picker.SelectionChanged+=(_,_)=>{
            if(!picking && picker.SelectedItem is ProjectItem p)Navigate(p.Id,0);
            if(!picking && picker.SelectedItem is SpaceProject project)SelectSpace(project);
        };
        picker.DisplayMemberPath=nameof(ProjectItem.Name);
        SizeChanged+=(_,e)=>{
            bool narrow=e.NewSize.Width<780;
            split.ColumnDefinitions[0].Width=new(narrow?0:Math.Clamp(e.NewSize.Width*.245,194,292));
            split.ColumnDefinitions[1].Width=new(narrow?0:14);
            if(compact==narrow){DrawTabs();return;}
            compact=narrow;
            timing.Visibility=narrow?W.Visibility.Collapsed:W.Visibility.Visible;
            picker.Visibility=narrow?W.Visibility.Visible:W.Visibility.Collapsed;
            DrawTabs();
            if(!spaceActive && snapshot!=null)Render(false);
        };
        if(preview)OpenSpace();
        else Empty("正在读取项目记录");
    }
    void Empty(string hint){
        if(stamp==hint)return;
        message="";snapshot=null;stamp=hint;DrawTabs();
        if(spaceActive)return;
        picker.ItemsSource=null;list.Children.Clear();body.Children.Clear();
        timing.Text="本机观察";notice.Text="";
        Push(list,Text("  已监测项目",13,Muted,true));
        var empty=Section(body,hint);
        Push(empty,Text("数据由本机观察程序提供。工作台只读取展示快照，不启动采样或调用智能体。",13,Muted,false,true));
        Push(empty,Text("数据源配置　"+store.Source,12,Muted,false,true));
    }
    internal Task RefreshAsync(bool force)=>Dispatcher.InvokeAsync(()=>ReadAsync(force)).Task.Unwrap();
    async Task ReadAsync(bool force,ProjectFeedback? saved=null,bool afterDecision=false){
        if(reading || (saving && saved==null && !afterDecision))return;
        if(spaceActive && (force || spaceRevision!=spaceStore.Revision() || spaceStale!=SpaceStale()))OpenSpace();
        reading=true;
        try{
            var data=await Task.Run(read);
            if(data==null){Empty("尚未连接项目观察");badge(0,"");return;}
            var f=data.Feed;
            var state=string.Join("/",f.Projects.Select(p=>Health(f,p,Now)+Resolution.Expired(f,p,Now)));
            var id=data.Fingerprint+state+(data.DecisionStamp??"unavailable");
            if(id==stamp && !force)return;
            if(snapshot?.Feed.Start!=f.Start || !f.Projects.Any(p=>p.Id==selected)){
                selected=f.Projects[0].Id;tab=0;shown=20;
            }
            if(stamp!=id)message="";
            snapshot=data;stamp=id;
            confirmation=saved;
            try{Render(false);}finally{confirmation=null;}
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or ArgumentException or InvalidDataException or NotSupportedException){
            Empty("读取失败，请检查展示快照或反馈文件");
            badge(0,"项目数据读取失败");
        }finally{reading=false;}
    }
    IEnumerable<ProjectFeedback> History(ProjectItem p)=>snapshot!.History.Reverse()
        .Where(x=>x.Trial==snapshot.Feed.Start && x.Project==p.Id);
    ProjectFeedback? Last(ProjectItem p,string target)=>History(p).FirstOrDefault(i=>i.Subject==target);
    static string Versioned(string id,params string[] content)=>id+"/"+Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(content)));
    // Sampling counters are not part of a judgment on a project's stated direction.
    static string Key(ProjectItem p)=>Versioned("project",p.Name,p.Goal,p.Status,p.NextStep);
    static string Key(ProjectIssue issue){
        var key=Versioned("issue/"+issue.Id,
            issue.Time.ToString(System.Globalization.CultureInfo.InvariantCulture),issue.Title,issue.Body,issue.Evidence);
        // Keep legacy feedback for plain issues. A new comparison is new evidence.
        return issue.Comparison is {} c ? Versioned("issue/"+issue.Id,key,
            c.Heading,c.LeftLabel,c.Left,c.RightLabel,c.Right,c.Meaning,c.Action,c.Source,c.Detail,c.Location) : key;
    }
    internal static string ReviewKey(ProjectReview r)=>Versioned("review/"+r.Id,
        r.Title,r.Time.ToString(System.Globalization.CultureInfo.InvariantCulture),r.Model,r.State,r.Summary,r.Diff,r.Evidence);
    bool Pending(ProjectItem p,ProjectIssue issue)=>issue.Resolution is {} r ?
        r.NeedsInput && !snapshot!.Waiting(p,r) : Last(p,Key(issue))?.Choice is null or "需要进一步调查" or "遗漏重要事项";
    int Count(ProjectItem p)=>p.Issues.Count(i=>Pending(p,i));
    internal void Navigate(string project,int section,string issue=""){
        if(saving)return;
        spaceActive=false;
        focusedIssue=issue;
        selected=project;tab=section;shown=20;message="";Render(true);
    }
    void Render(bool top){
        var feed=snapshot!.Feed;
        var count=feed.Projects.Sum(Count);
        bool warning=feed.Projects.Any(p=>Health(feed,p,Now) is not ("观察中" or "已停止"));
        badge(count,warning?"项目观察异常，请检查":count>0?$"{count} 项待确认":"");
        if(spaceActive){DrawTabs();return;}
        bool ended=feed.Stopped||Now>=feed.End;
        bool stale=feed.Projects.Any(p=>Health(feed,p,Now)=="数据过期");
        timing.Foreground=stale?Amber:Muted;
        timing.Text=stale?"数据过期  ·  上次更新 "+When(feed.Generated):ended?"已停止  ·  末次更新 "+When(feed.Generated):
            "每 30 分钟核对  ·  下轮 "+When(feed.Next)+"  ·  截止 "+When(feed.End);
        list.Children.Clear();body.Children.Clear();
        var caption=Text($"  监测项目   {feed.Projects.Length}",13,Muted,true);
        caption.Margin=new(2,7,0,13);list.Children.Add(caption);
        foreach(var p in feed.Projects){
            var active=p.Id==selected;
            int n=Count(p);
            var col=new C.StackPanel();
            var name=Text(p.Name,15,active?Blue:Ink,true,true);
            Push(col,name,7);
            string state=Health(feed,p,Now);
            Push(col,Text(state+"  ·  "+When(p.Cut),12,state=="观察中"?Green:Amber),7);
            Push(col,Text(state=="数据过期"?"上次采样后，尚未收到新的项目记录。":p.Status,12,Muted,false,true),9);
            var flag=Pill(n==0?"暂无待确认":$"{n} 项待确认",n>0?Amber:Muted,n>0?Warm:Soft);
            col.Children.Add(flag);
            var button=Button(col,()=>Navigate(p.Id,0),active?Tint:White);
            button.Padding=new(12,13,12,13);
            button.BorderBrush=active?Paint("A7C6FC"):Line;
            W.Automation.AutomationProperties.SetName(button,p.Name);
            Push(list,button,9);
        }
        var current=Current;
        picking=true;
        picker.ItemsSource=feed.Projects;picker.SelectedItem=current;
        picking=false;
        DrawTabs();
        switch(tab){
            case 0:Overview(current);break;
            case 1:Changes(current);break;
            case 2:Issues(current);break;
            case 3:Reviews(current);break;
            case 4:Records(current);break;
        }
        if(top)detail.ScrollToTop();
        UpdateNotice(message);
    }
    void DrawTabs(){
        toolbar.Children.Clear();
        bool small=ActualWidth<1060;
        string[] labels=small?["概览","变化","待确认","复盘","记录"]:Tabs;
        int pending=snapshot==null?0:Count(Current);
        for(int i=0;i<=Tabs.Length;i++){
            int next=i;
            bool space=i==Tabs.Length;
            bool active=space?spaceActive:!spaceActive && snapshot!=null && i==tab;
            string label=space?"空间与归档":labels[i]+(i==2 && pending>0?"  "+pending:"");
            var title=Text(label,13,active?Blue:Muted,active);
            title.HorizontalAlignment=W.HorizontalAlignment.Center;
            var b=Button(title,()=>{if(space)OpenSpace();else Navigate(selected,next);},active?Tint:White);
            b.Padding=new(2,4,2,4);
            b.IsEnabled=space || snapshot!=null;
            Add(toolbar,b,i);
        }
    }
    void UpdateNotice(string value){
        message=value;
        if(snapshot==null)return;
        var current=Current;
        var feed=snapshot.Feed;
        var footer=message!=""?message:(current.Issues.Any(i=>i.Resolution!=null)?"仅更新 Polaris 项目记录并调查，不改业务原件":
            "仅在本机记录判断，不会修改项目文件或自动派工")+"  ·  快照 "+When(feed.Generated);
        notice.Text=compact?Health(feed,current,Now)+"  ·  "+When(current.Cut)+"  ·  "+footer:footer;
    }
    void Overview(ProjectItem p){
        var intro=Section(body,p.Name);
        Push(intro,Text(Health(snapshot!.Feed,p,Now)=="数据过期"?"上次采样时的记录  ·  "+p.Status:p.Status,15,Blue,true,true),14);
        var metrics=Grid(-1,-1,-1,-1);
        void Metric(int i,string label,string value){
            var stack=new C.StackPanel();
            Push(stack,Text(value,19,Ink,true),2);
            stack.Children.Add(Text(label,12,Muted));
            Add(metrics,stack,i);
        }
        Metric(0,"已采样轮次",p.Rounds.ToString("N0"));Metric(1,"清单文件",p.Files.ToString("N0"));
        Metric(2,"缺失窗口",p.Missing.ToString("N0"));Metric(3,"读取异常",p.Errors.ToString("N0"));
        Push(intro,new C.Border{Background=Soft,CornerRadius=new(8),Padding=new(14,11,14,11),Child=metrics},14);
        Push(intro,Text("目标　"+p.Goal,13,Ink,false,true));
        Push(intro,Text("下一步　"+p.NextStep,13,Ink,false,true),0);
        var focus=Section(body,"需要确认");
        foreach(var i in p.Issues.Where(x=>Pending(p,x)).Take(3)){
            var line=Grid(-1,0);
            Add(line,Text(i.Resolution?.Question??i.Comparison?.Heading??i.Title,14,Ink,true,true),0);
            Add(line,Text(i.Resolution is {} r?r.Status+"  ›":i.Comparison==null?"查看依据  ›":"查看对照  ›",13,Blue),1);
            Push(focus,Button(line,()=>Navigate(p.Id,2,i.Id),Warm),5);
        }
        if(Count(p)==0)Push(focus,Text("暂无待确认事项。可以在这里补充观察遗漏。",13,Muted,false,true));
        Feedback(focus,Key(p),"目标与阶段");
        var source=Section(body,"采样与来源");
        Push(source,Text($"最近核对  {When(p.Cut)}　　计划复盘  {When(p.ReviewDue)}",13,Ink,false,true));
        Push(source,Text($"可归属终答　Codex {p.Codex} 条　Claude {p.Claude} 条　其他客户端与人工操作通过文件变化补查",13,Ink,false,true));
        Push(source,Text(p.Note,12,Muted,false,true),0);
    }
    void Changes(ProjectItem p){
        var updates=p.Highlights??p.Changes;
        var info=Section(body,"最近变化");
        var latest=p.Cut==0?"尚未取得采样":"最近核对  "+When(p.Cut);
        if(p.Missing>0)latest+=$"   ·   有 {p.Missing} 个时段未采到数据";
        Push(info,Text(latest,13,p.Missing>0?Amber:Muted,false,true),0);
        if(p.Reviews.FirstOrDefault() is {State:"已生成候选"} review && p.Status.Length>0){
            var link=Grid(-1,12,0);
            Add(link,Text(p.Status,14,Ink,false,true),0);
            Add(link,Text("查看复盘  ›",13,Blue,true),2);
            var open=Button(link,()=>Navigate(p.Id,3),Soft);
            open.Margin=new(0,9,0,0);
            W.Automation.AutomationProperties.SetName(open,review.Title+"，查看复盘");
            info.Children.Add(open);
        }
        if(updates.Length==0){
            var empty=Section(body,p.Cut==0?"暂无已记录的变化":"已采样时段内暂无可展示的项目变动");
            var before=p.Changes.FirstOrDefault(x=>x.Kind=="接入前资料");
            if(before!=null)Push(empty,Text(before.Title+"，已计入接入时的资料清单。",13,Muted,false,true),6);
            foreach(var issue in p.Issues.Where(i=>Pending(p,i) && i.HasPictures).Take(3)){
                var link=Grid(-1,10,0);
                Add(link,Text(issue.Resolution?.Question??issue.Comparison?.Heading??issue.Title,14,Ink,true,true),0);
                Add(link,Text("查看对照图  ›",13,Blue,true),2);
                Push(empty,Button(link,()=>Navigate(p.Id,2,issue.Id),Tint),0);
            }
        }
        foreach(var c in updates.OrderByDescending(c=>c.Time).Take(shown)){
            var line=new C.StackPanel();
            var head=Grid(0,10,-1);
            Add(head,Pill(c.Kind,Blue,Tint),0);
            Add(head,Text(When(c.Time)+"  记录",12,Muted),2);
            Push(line,head,7);
            Push(line,Text(c.Title,16,Ink,true,true),6);
            if(c.Body!="")Push(line,Text(c.Body,14,Muted,false,true),0);
            if(!string.IsNullOrWhiteSpace(c.Evidence)){
                var panel=new C.StackPanel{Margin=new(0,8,0,0)};
                Expand(panel,"查看变更依据",c.Evidence);
                line.Children.Add(panel);
            }
            Push(body,Box(line,pad:16),10);
        }
        if(updates.Length>shown)Push(body,Button(Text("再看 20 条",13,Blue),()=>{shown+=20;Render(false);}));
    }
    static void Expand(C.Panel parent,string label,string content,bool open=false){
        var expander=new C.Expander{Header=label,FontSize=13,Foreground=Blue,Padding=new(0,5,0,5)};
        expander.Expanded+=(_,_)=>expander.Content??=new C.TextBox{
            Text=string.IsNullOrWhiteSpace(content)?"未提供":content,IsReadOnly=true,TextWrapping=W.TextWrapping.Wrap,
            Background=Soft,Foreground=Ink,BorderThickness=new(0),Padding=new(11),Margin=new(0,6,0,0),
            FontSize=13,IsReadOnlyCaretVisible=true,VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,MaxHeight=420};
        expander.IsExpanded=open;
        Push(parent,expander,9);
    }
    void Issues(ProjectItem p){
        if(p.Issues.Length==0){
            var empty=Section(body,"暂无待确认事项");
            Feedback(empty,Key(p),"目标与阶段");
        }
        // Avoid decoding an entire project's archive when entering this tab.
        int previews=0;
        foreach(var issue in p.Issues.OrderByDescending(x=>x.Id==focusedIssue).ThenByDescending(x=>Pending(p,x))){
            IssueCard(p,issue,issue.HasPictures && previews++<2);
        }
    }
    void Reviews(ProjectItem p){
        var summary=Section(body,"独立分析记录");
        Push(summary,Text("先查档形成初判，再与原记录及执行者陈述对照。预检与每日复盘分开计数。",13,Muted,false,true),0);
        if(p.Reviews.Length==0)Push(summary,Text("等待首份报告",13,Muted));
        foreach(var r in p.Reviews.OrderByDescending(r=>r.Time)){
            var card=Section(body,r.Title+"    "+When(r.Time));
            Push(card,Text(r.State,13,r.State=="已生成候选"?Green:Amber,true,true));
            Push(card,Text(r.Summary,14,Ink,false,true));
            Push(card,Text($"请求模型 {r.Model}　查档 {r.Calls} 次　用时 {r.Seconds:N0} 秒",12,Muted,false,true),4);
            Push(card,Text($"Tokens　输入 {r.Input:N0}（含缓存 {r.Cached:N0}）　输出 {r.Output:N0}",12,Muted,false,true));
            if(string.IsNullOrWhiteSpace(r.Summary) || string.IsNullOrWhiteSpace(r.Diff))continue;
            Expand(card,"查看分析与候选差异",r.Diff);
            Expand(card,"查看引用原文",r.Evidence);
            if(r.State is "留作观察" or "已生成候选")Feedback(card,ReviewKey(r),r.Title);
        }
    }
    void Records(ProjectItem p){
        var docs=Section(body,"项目记录快照");
        Push(docs,Text("显示分析时读取的节选。空白底稿、过期建议和候选均未经正式确认。",13,Muted,false,true));
        foreach(var d in p.Records)Expand(docs,d.Title,d.Body);
        if(p.Records.Length==0)Push(docs,Text("当前没有可用底稿",13,Muted));
        var revisions=Section(body,"拟追加到副本的内容");
        foreach(var r in p.Reviews.OrderByDescending(r=>r.Time))Expand(revisions,r.Title+" · "+r.State,r.Diff);
        if(p.Reviews.Length==0)Push(revisions,Text("尚未生成建议",13,Muted));
        var responses=Section(body,"本机反馈记录");
        foreach(var item in History(p)){
            Push(responses,Text($"{When(item.Time)}    {item.Title}   ·   {item.Choice}",13,Ink,true,true),4);
            if(item.Note!="")Push(responses,Text(item.Note,13,Muted,false,true));
        }
        if(!History(p).Any())Push(responses,Text("还没有反馈",13,Muted));
    }
}
