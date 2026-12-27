using W=System.Windows;
using C=System.Windows.Controls;
using M=System.Windows.Media;
using static System.Windows.GridUnitType;
namespace Workspace;

internal sealed class HubBoard:C.Grid
{
    static M.Brush Paint(string hex){
        var b=new M.SolidColorBrush((M.Color)M.ColorConverter.ConvertFromString("#"+hex));
        b.Freeze();return b;
    }
    static readonly M.Brush Ink=Paint("192940"),Muted=Paint("60718A"),Blue=Paint("215DCA"),Tint=Paint("EBF3FF"),
        Line=Paint("E0E7F1"),White=M.Brushes.White,Amber=Paint("A35D07"),Red=Paint("B73736"),Green=Paint("147960");
    static readonly C.ControlTemplate ButtonStyle=(C.ControlTemplate)W.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
          <Border CornerRadius="7" Background="{TemplateBinding Background}" Padding="{TemplateBinding Padding}"
                  BorderThickness="1" BorderBrush="{TemplateBinding BorderBrush}" x:Name="box" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <ContentPresenter VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="box" Property="BorderBrush" Value="#8DB7FA"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="box" Property="BorderBrush" Value="#215DCA"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="box" Property="Opacity" Value="0.5"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    static C.TextBlock Text(string value,double size=13,M.Brush? ink=null,bool bold=false,bool wrap=false)=>new(){
        Text=value,FontSize=size,Foreground=ink??Ink,FontWeight=bold?W.FontWeights.SemiBold:W.FontWeights.Normal,
        TextTrimming=wrap?W.TextTrimming.None:W.TextTrimming.CharacterEllipsis,
        TextWrapping=wrap?W.TextWrapping.Wrap:W.TextWrapping.NoWrap,VerticalAlignment=W.VerticalAlignment.Center};
    static C.Grid Grid(params double[] sizes){
        var grid=new C.Grid();
        foreach(var n in sizes)grid.ColumnDefinitions.Add(new(){Width=n==0?W.GridLength.Auto:n<0?new(-n,Star):new(n)});
        return grid;
    }
    static void Add(C.Grid grid,W.UIElement view,int col,int row=0){
        SetColumn(view,col);SetRow(view,row);grid.Children.Add(view);
    }
    static C.Border Box(W.UIElement child,M.Brush? color=null,int pad=0)=>new(){
        Child=child,CornerRadius=new(11),Background=color??White,Padding=new(pad),BorderThickness=new(1),BorderBrush=Line};
    static C.Button Button(object content,Action click,M.Brush? fill=null){
        var button=new C.Button{Template=ButtonStyle,Content=content,Background=fill??White,BorderBrush=M.Brushes.Transparent,
            Cursor=System.Windows.Input.Cursors.Hand,Padding=new(10,7,10,7)};
        button.Click+=(_,_)=>click();
        return button;
    }
    static C.ScrollViewer Scroll(C.StackPanel content)=>new(){Content=content,VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=C.ScrollBarVisibility.Disabled};
    static string Single(string s)=>s.Replace('\n',' ').Replace('\r',' ').Trim();
    static M.Brush ColorOf(string state)=>state switch{"mine"=>Amber,"unknown"=>Red,"done" or "closed"=>Green,
        "claimed" or "answered"=>Blue,_=>Muted};
    readonly C.Grid metrics=Grid(-1,-1,-1,-1);
    readonly C.StackPanel list=new(),detail=new();
    readonly C.TextBlock sync=Text("等待连接",12,Muted),foot=Text("",12,Muted);
    readonly C.TextBox search=new(){FontSize=13,Padding=new(7,4,7,4),BorderBrush=Line,VerticalAlignment=W.VerticalAlignment.Center,
        ToolTip="搜索任务、智能体或运行节点"};
    readonly C.Button[] tabs=new C.Button[3];
    readonly C.ScrollViewer listScroll,detailScroll;
    readonly C.Grid split=Grid(-1.35,14,-1);
    readonly C.Border left,right;
    HubSnapshot data=new([],[]);
    HubItem[] items=[];
    DateTimeOffset asOf;
    string filter="",key="",message="",messageKey="",detailState="";
    int tab;
    bool online,compact,showDetail,sending;
    long focusCard;
    readonly Func<HubCard,int?,string,Task<string>> answer;
    readonly Dictionary<long,(int? Choice,string Draft)> drafts=[];
    // ElementHost sizes its direct child to the whole slot. Keep the page insets inside it.
    internal C.Border Frame(){
        var frame=new C.Border{Child=this,Background=Background,UseLayoutRounding=true};
        frame.SizeChanged+=(_,e)=>{
            double gutter=Math.Clamp(e.NewSize.Width*.024,14,40);
            frame.Padding=new W.Thickness(gutter,10,gutter,18);
        };
        return frame;
    }
    internal HubBoard(Action refresh,Func<HubCard,int?,string,Task<string>> answer){
        this.answer=answer;
        W.Documents.TextElement.SetFontFamily(this,new M.FontFamily("Microsoft YaHei UI"));
        UseLayoutRounding=true;
        Background=Paint("F5F7FB");
        MaxWidth=1664;
        foreach(var h in new W.GridLength[]{new(52),new(78),new(14),new(1,Star)})RowDefinitions.Add(new(){Height=h});
        var head=Grid(134,-1,0);
        Add(head,Text("中台进度",23,Ink,true),0);Add(head,sync,1);
        var refreshButton=Button(Text("↻  刷新",13,Blue),refresh);
        refreshButton.VerticalAlignment=W.VerticalAlignment.Center;
        Add(head,refreshButton,2);
        Add(this,head,0);Add(this,Box(metrics,pad:5),0,1);Add(this,split,0,3);
        var column=new C.Grid();
        foreach(var h in new W.GridLength[]{new(50),new(30),new(1,Star),new(32)})column.RowDefinitions.Add(new(){Height=h});
        var tool=Grid(0,0,0,-1);
        foreach(var i in Enumerable.Range(0,3)){
            tabs[i]=Button("",()=>{tab=i;filter="";search.Clear();RefreshList(true);});
            Add(tool,tabs[i],i);
        }
        var searchGrid=Grid(0,-1);
        Add(searchGrid,Text("搜索  ",12,Muted),0);Add(searchGrid,search,1);
        searchGrid.Margin=new(6,0,6,0);Add(tool,searchGrid,3);
        search.TextChanged+=(_,_)=>RefreshList(true);
        var heads=RowGrid();
        string[] labels=["事项 / 最近进展","执行智能体","状态","更新"];
        for(int i=0;i<4;i++)Add(heads,Text(labels[i],12,Muted),i);
        heads.Margin=new(12,0,29,0);
        listScroll=Scroll(list);detailScroll=Scroll(detail);
        foot.Margin=new(10,0,0,0);
        Add(column,tool,0);Add(column,heads,0,1);Add(column,listScroll,0,2);Add(column,foot,0,3);
        left=Box(column,pad:5);right=Box(detailScroll,pad:12);
        Add(split,left,0);Add(split,right,2);
        SizeChanged+=(_,_)=>{compact=ActualWidth<814;LayoutPanels();};
        RefreshList();
    }
    static C.Grid RowGrid()=>Grid(-1,121,63,45);
    void LayoutPanels(){
        left.Visibility=compact && showDetail?W.Visibility.Collapsed:W.Visibility.Visible;
        right.Visibility=compact && !showDetail?W.Visibility.Collapsed:W.Visibility.Visible;
        SetColumnSpan(left,compact?3:1);SetColumn(right,compact?0:2);SetColumnSpan(right,compact?3:1);
        back.Visibility=compact?W.Visibility.Visible:W.Visibility.Collapsed;
    }
    C.Button back=null!;
    internal void Update(HubSnapshot snapshot,bool connected,string status){
        sync.Text=status;sync.Foreground=connected?Muted:Red;
        // An unchanged (cached) successful snapshot can still cross the quiet threshold.
        var now=DateTimeOffset.Now;
        var changed=!ReferenceEquals(data,snapshot) || online!=connected
            || connected && items.Any(x=>x.Quiet(asOf)!=x.Quiet(now));
        if(connected)asOf=now;
        online=connected;
        if(!changed)return;
        data=snapshot;items=data.Items().OrderByDescending(x=>x.Time).ToArray();
        RefreshList();
    }
    internal void Locate(long id){
        tab=0;filter="";search.Clear();focusCard=id;
        var found=items.FirstOrDefault(x=>x.Cards.Any(c=>c.Id==id));
        if(found==null)return;
        key=found.Key;showDetail=true;RefreshList(true);
        listScroll.ScrollToVerticalOffset(Array.IndexOf(displayed,found)*70);
    }
    HubItem[] displayed=[];
    static string Clock(DateTimeOffset t)=>t.LocalDateTime.ToString(t.LocalDateTime.Date==DateTime.Today?"HH:mm:ss":"MM-dd HH:mm:ss");
    static string Times(HubRun run)=>"运行心跳  "+(run.Heartbeat is {} beat?Clock(beat):"暂无记录")+"     ·     "+
        (run.Progress is {} at?"有效进展  "+Clock(at):"暂无有效进展");
    const string QuietHint="超过 10 分钟未见新进展";
    void RefreshList(bool reset=false){
        metrics.Children.Clear();
        string[] ids=["mine","claimed","queued","unknown"], names=["等我处理","执行中","排队中","需核查"];
        string[] hints=["请示和确认","智能体已接单","等待领取或重试","执行结果未知"];
        for(int i=0;i<4;i++){
            string id=ids[i];
            var tile=Grid(0,-1);
            var count=Text(items.Count(x=>x.State==id).ToString(),25,ColorOf(id),true);
            count.Margin=new(0,0,12,0);Add(tile,count,0);
            Add(tile,new C.StackPanel{VerticalAlignment=W.VerticalAlignment.Center,Children={
                Text(names[i],14,Ink,true),Text(hints[i],11,Muted)}},1);
            Add(metrics,Button(tile,()=>{filter=filter==id?"":id;tab=0;showDetail=false;RefreshList(true);},
                filter==id?Tint:White),i);
        }
        string[] titles=["全部事项","已结束","运行记录"];
        for(int i=0;i<3;i++){
            bool active=tab==i&&filter=="";
            tabs[i].Content=Text(titles[i],13,active?Blue:Muted,active);
            tabs[i].Background=active?Tint:White;
        }
        string q=search.Text.Trim();
        displayed=items.Where(x=>x.Matches(q)&&(filter!=""?x.State==filter:tab switch{
            1=>x.State is "done" or "cancelled" or "closed",
            2=>x.Run!=null,
            _=>x.State!="nothing" || x.Cards.Length>0 || q!=""
        })).OrderByDescending(x=>tab==0 && x.State=="mine").ThenByDescending(x=>tab==0 && x.State is "claimed" or "unknown" or "queued").ToArray();
        var selected=displayed.FirstOrDefault(x=>x.Key==key)??displayed.FirstOrDefault();
        key=selected?.Key??"";
        var pos=reset?0:listScroll.VerticalOffset;
        list.Children.Clear();
        foreach(var item in displayed){
            bool chosen=item==selected;
            var grid=RowGrid();
            var title=tab==2?"#"+item.Run!.Id+"  "+item.Run.Title:item.Title;
            var name=Text(Single(title),14,chosen?Blue:Ink,true);
            name.ToolTip=title;
            bool running=item.Run?.State=="claimed",blocked=item.State=="claimed" && item.Blocked;
            var summary=Text(Single(item.Brief),12,blocked?Amber:Muted);summary.Margin=new(0,running?2:5,0,0);
            summary.ToolTip=item.Brief;
            Add(grid,new C.StackPanel{Margin=new(0,0,9,0),VerticalAlignment=W.VerticalAlignment.Center,Children={name,summary}},0);
            var agent=Text(item.Agent,13,Ink,true);
            var source=Text(item.Source,11,Muted);source.Margin=new(0,5,0,0);
            Add(grid,new C.StackPanel{ToolTip=item.Agent+" · "+item.Source,Margin=new(0,0,5,0),
                VerticalAlignment=W.VerticalAlignment.Center,Children={agent,source}},1);
            Add(grid,Text(tab==2 && !blocked?RunLabel(item.Run!):item.Label,12,blocked?Amber:ColorOf(item.State),true),2);
            Add(grid,Text(item.Time.LocalDateTime.ToString(item.Time.LocalDateTime.Date==DateTime.Today?"HH:mm":"MM-dd"),12,Muted),3);
            W.UIElement content=grid;
            if(running){
                bool quiet=online && item.Quiet(asOf);
                var times=Text(Times(item.Run!)+(quiet?"     ·     "+QuietHint:""),11,quiet?Amber:Muted);
                times.Margin=new(0,3,0,0);times.ToolTip=times.Text;
                content=new C.StackPanel{Children={grid,times}};
            }
            var b=Button(content,()=>{key=item.Key;focusCard=0;showDetail=true;RefreshList();detailScroll.ScrollToTop();},chosen?Tint:White);
            if(running)b.Padding=new(10,3,10,3);
            b.Height=70;list.Children.Add(b);
        }
        if(displayed.Length==0)list.Children.Add(Text(online?"  没有匹配的记录":"  尚无可用记录",14,Muted));
        listScroll.ScrollToVerticalOffset(pos);
        foot.Text=displayed.Length+" 条 · 最近运行及未结事项"+(tab==0&&filter==""&&q==""?"  ·  例行空轮次见运行记录":"");
        ShowDetail(selected,reset);
    }
    static string RunLabel(HubRun run)=>run.State switch{
        "nothing"=>"无事可做","done"=>"已完成","cancelled"=>"已停止","queued"=>"排队中","claimed"=>"执行中","unknown"=>"待核查",_=>run.State};
    void ShowDetail(HubItem? item,bool reset){
        // Avoid stealing focus from a reply when another task changes.
        bool quiet=online && item?.Quiet(asOf)==true;
        var state=System.Text.Json.JsonSerializer.Serialize(new{item,focusCard,online,sending,message,messageKey,quiet});
        if(!reset && state==detailState)return;
        detailState=state;
        double pos=reset?0:detailScroll.VerticalOffset;
        detail.Children.Clear();
        back=Button(Text("‹  返回列表",13,Blue),()=>{showDetail=false;LayoutPanels();});
        detail.Children.Add(back);LayoutPanels();
        if(item==null)return;
        void LineOf(string s,int size=13,M.Brush? ink=null,bool bold=false,int gap=7){
            if(string.IsNullOrWhiteSpace(s))return;
            var t=Text(s,size,ink,bold,true);t.Margin=new(6,gap,8,0);detail.Children.Add(t);
        }
        var run=item.Run;
        LineOf(item.Label+(run==null?"":"    ·    运行 #"+run.Id),13,item.Blocked?Amber:ColorOf(item.State),true);
        LineOf(item.Title,19,Ink,true);
        LineOf(run?.Rule??item.Lead!.Rule,12,Muted);
        var role=run?.State=="queued"?(run.Attempts>0?"上次接单":"待接单"):run?.State=="unknown"?"上次接单":"执行智能体";
        LineOf(role+"    "+item.Agent+"    "+item.Source,13,Ink,true);
        if(run!=null && run.AgentId!=item.Agent)LineOf("智能体 ID   "+run.AgentId,12,Muted);
        if(run?.Seen is {} seen){
            bool stale=online && asOf-seen>TimeSpan.FromMinutes(3);
            LineOf("节点最近在线   "+Clock(seen)+(stale?"   ·   已超过 3 分钟":""),12,stale?Amber:Muted);
        }
        var current=item.Current;
        if(item.Pending==null || current!=null){
            var panel=new C.StackPanel();
            var header=current?.Kind switch{
                null=>"当前进展","start"=>"当前步骤","activity"=>"工具活动（不计入进展）",_=>HubItem.StepLabel(current)};
            panel.Children.Add(Text(header,13,item.Blocked?Amber:Blue,true));
            panel.Children.Add(Text(current?.Title??item.Brief,14,Ink,false,true));
            foreach(var kind in new[]{"done","result"}){
                var latest=item.Steps.LastOrDefault(s=>s.Kind==kind);
                if(latest==null || latest==current || latest.Title==item.Brief)continue;
                var line=Text(HubItem.StepLabel(latest)+"   "+latest.Title,13,Ink,false,true);
                line.Margin=new(0,5,0,0);panel.Children.Add(line);
            }
            var box=Box(panel,item.Blocked?Paint("FFF5E6"):Tint,13);
            box.Margin=new(4,14,7,5);detail.Children.Add(box);
        }
        if(current==null && item.Phase is {Kind:"blocked"} stopped)
            LineOf("本轮阻断原因   "+stopped.Title,13,Amber,true,12);
        if(run!=null && (run.State=="claimed" || run.Heartbeat!=null || run.Progress!=null || item.Steps.Length>0)){
            LineOf(Times(run),12,Muted);
            if(quiet)LineOf(QuietHint,12,Amber);
        }
        if(message!="" && item.Key==messageKey)LineOf(message,13,Blue,true);
        foreach(var card in item.Cards.OrderByDescending(c=>c.Id==focusCard).ThenByDescending(c=>c.State=="open")){
            LineOf((card.Kind=="ask"?"请示":"通知")+"  #"+card.Id+"  ·  "+(card.State switch{
                "open"=>"等我处理","decided"=>"已答复，等待结果","done"=>"已完成",_=>"已结案"}),13,card.State=="open"?Amber:Muted,true,14);
            if(card.Title!=item.Title)LineOf(card.Title,15,Ink,true);
            LineOf(card.Body);
            if(card.State=="open")ShowForm(card);
            else{
                if(card.Response.Length>0)LineOf("答复   "+card.Response,13,Blue);
                LineOf(card.Result,13,Green);
            }
            foreach(var next in card.Follow){
                var target=items.FirstOrDefault(x=>x.Run?.Id==next);
                if(target!=null)detail.Children.Add(Button(Text("查看后续运行 #"+next+"  ·  "+target.Label+"  ›",13,Blue),()=>{
                    search.Clear();tab=2;filter="";key=target.Key;showDetail=true;RefreshList(true);
                    listScroll.ScrollToVerticalOffset(Array.IndexOf(displayed,target)*70);
                }));
            }
        }
        LineOf("执行时间线",16,Ink,true,18);
        var events=new List<(DateTimeOffset At,string Title,string Info)>();
        void Event(DateTimeOffset? at,string title,string info=""){if(at.HasValue)events.Add((at.Value,title,info));}
        if(run!=null){
            foreach(var e in run.Events)Event(e.Time,"触发事件",e.Title);
            Event(run.Created,"进入队列",run.Rule);
            Event(run.Claimed,"智能体领取",item.Agent+"  ·  "+item.Source);
            if(run.Attempts>0)LineOf("此前失败   "+run.Attempts+" 次",12,Muted);
            if(run.State=="queued" && run.Error!="")LineOf("上次错误   "+run.Error,13,Red);
            foreach(var step in item.Steps)Event(step.Time,HubItem.StepLabel(step),step.Title);
            Event(run.Ended,RunLabel(run),run.Error!=""?run.Error:run.Summary);
        }
        foreach(var c in item.Cards){
            Event(c.Created,c.Kind=="ask"?"发出请示":"发出通知",c.Title);
            Event(c.Decided,"已答复",c.Response);
            Event(c.Closed,c.State=="done"?"已完成":"通知结束",c.Result);
        }
        foreach(var e in events.AsEnumerable().Reverse().OrderByDescending(x=>x.At)){
            LineOf("●   "+Clock(e.At)+"    "+e.Title,13,Blue,true,12);LineOf(e.Info,12,Muted,false,3);
        }
        var untimed=item.Steps.Where(s=>!s.Time.HasValue).ToArray();
        if(untimed.Length>0){
            LineOf("未记录时间",13,Muted,true,14);
            foreach(var step in untimed)LineOf(HubItem.StepLabel(step)+"   "+step.Title,12,Muted);
        }
        detailScroll.ScrollToVerticalOffset(pos);
    }
    void ShowForm(HubCard card){
        var panel=new C.StackPanel();
        var box=Box(panel,Paint("FFF5E6"),12);box.Margin=new(4,10,7,4);detail.Children.Add(box);
        bool ask=card.Kind=="ask";
        drafts.TryGetValue(card.Id,out var saved);
        int? choice=saved.Choice;
        var input=new C.TextBox{Text=saved.Draft??"",Padding=new(6),MinHeight=46,MaxHeight=130,TextWrapping=W.TextWrapping.Wrap,
            AcceptsReturn=true,VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,BorderBrush=Line,Margin=new(0,6,0,9)};
        var send=Button(Text(ask?"提交答复":"已处理并结案",13,White,true),()=>Submit(card,choice,input.Text),Blue);
        void Validate(){
            drafts[card.Id]=(choice,input.Text);
            send.IsEnabled=online&&!sending&&(!ask||choice.HasValue||!string.IsNullOrWhiteSpace(input.Text));
        }
        if(ask)for(int i=0;i<card.Options.Length;i++){
            int index=i;
            var option=new C.RadioButton{Content=Text(card.Options[i]+(card.Recommend==i?"   · 推荐":""),13,Ink,false,true),
                IsChecked=choice==i,Margin=new(0,3,2,7)};
            option.Checked+=(_,_)=>{choice=index;input.Clear();Validate();};panel.Children.Add(option);
            input.TextChanged+=(_,_)=>{if(input.Text.Length>0)option.IsChecked=false;};
        }
        panel.Children.Add(Text(ask?"或输入自定义答复":"处理说明（选填，确认后同步结案）",12,Muted));
        input.TextChanged+=(_,_)=>{if(input.Text.Length>0)choice=null;Validate();};
        panel.Children.Add(input);panel.Children.Add(send);Validate();
        if(!online)panel.Children.Add(Text("离线期间暂停提交",12,Red));
    }
    async void Submit(HubCard card,int? choice,string text){
        if(!online||sending)return;
        sending=true;messageKey=key;message="正在提交…";RefreshList();
        string result=await answer(card,choice,text);
        sending=false;
        message=result switch{
            "accepted"=>card.Kind=="ask"?"中台已接收答复，等待执行结果。":"中台已确认结案。",
            "stale"=>"卡片已更新，请核对最新状态。","invalid" or "rejected"=>"答复未被接受，请检查内容与通道权限。",
            _=>"回执不确定，请刷新核对。不会自动重发。"};
        if(result=="accepted")drafts.Remove(card.Id);
        RefreshList();
    }
}
